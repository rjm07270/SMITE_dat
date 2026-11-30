from asyncio import Lock
from asyncio.windows_events import NULL
import os
import shutil
from re import X, match
import string
from turtle import left, mode
from PyQt5 import QtWidgets, QtCore, QtGui
from PyQt5.QtCore import pyqtSignal, QObject
from PyQt5.QtWidgets import QShortcut
from PyQt5.QtGui import QPixmap, QImage, QKeySequence
import pygetwindow as gw
import pyautogui
import psutil
import statistics
from PIL import Image
import numpy as np
import sys
import time
import keyboard
import requests
import cv2
import time
from threading import Thread
from db import db
from SMITE import Item

from pyrect import TOP

class Worker(QtCore.QObject):
    update_signal = QtCore.pyqtSignal(object)  # Signal to send data to the main thread
    xCord=0
    yCord=0
    itemLocashions=[]

    def run(self, smite_titles):
        while True:
            game_window_found = False
            box =None
            for title in smite_titles:
                windows = gw.getWindowsWithTitle(title)
                for window in windows:
                    if not window.isMinimized:  # Check if the window is not minimized 
                        box = window.box
                        game_window_found = True
                        break

                if game_window_found:
                    break  # Exit the loop if a valid game window is found

            if not game_window_found:
                
                self.update_signal.emit(None)
            else:
                
                #left, top, width, height 
                # For testing, create a red square image
                left, top, width, height = box[0], box[1], box[2], box[3]  # Set the size of the square
                red_square = np.zeros((height, width, 3), dtype=np.uint8)
                red_square[:, :] = [0, 255, 0]  # Red color
                image = Image.fromarray(red_square)
                image = Image.new("RGBA", (width, height), (0, 0, 0, 0))
                #self.update_signal.emit(screenshot)  # Emit the signal with the screenshot
                self.xCord=left
                self.yCord=top
                self.update_signal.emit(image)
                
            time.sleep(1)  # Check every second

class GameOverlay(QtWidgets.QWidget):
    tab_down_key=False
    def __init__(self):
        super().__init__()
        tab_down_key=False
        self.initUI()
        self.isItemMenueUp = False
        sql = "SELECT ActiveFlag, ChildItemId, DeviceName, Glyph, IconId, ItemId, ItemTier, Price, RootItemId, StartingItem, Type, itemIcon_URL, ret_msg FROM items"
        raw_data=db.get(sql)
        #self.items_list = None
        self.items_list = [Item(*data) for data in raw_data]
        print("Done loading images")


    def initUI(self):
        self.setWindowTitle("Game Overlay")
        self.setGeometry(1, 1, 1, 1)
        self.setAttribute(QtCore.Qt.WA_TranslucentBackground)
        # Set window flags
        self.setWindowFlags(
            QtCore.Qt.FramelessWindowHint |  # Frameless window
            QtCore.Qt.WindowStaysOnTopHint |  # Always on top
            QtCore.Qt.WindowTransparentForInput  # Transparent for input
        )
        self.setStyleSheet("background: transparent;")
        self.show()

        self.worker = Worker()
        self.worker.update_signal.connect(self.set_image)

        self.thread = Thread(target=self.start_worker_thread)
        self.thread.daemon = True
        self.thread.start()
        
        keyboard.on_press_key("tab", self.on_tab_press)
        keyboard.on_release_key("tab", self.on_tab_press)
        
        keyboard.on_press_key("i", self.on_i_press)
        

    def start_worker_thread(self):
        smite_titles = ["Smite (64-bit, DX9)", "Smite (32-bit, DX9)", "Smite (64-bit, DX11)", "Smite (32-bit, DX11)"]
        self.worker.run(smite_titles)

    def set_image(self, image):
        
        if image:   
            if isinstance(image, QPixmap):
                pixmap = image
            elif hasattr(image, 'tobytes'):
                # Assuming 'image' is your PIL Image object
                if image.mode == "RGBA":
                    # Ensure the image is in RGBA format to include an alpha channel
                    qimage = QImage(image.tobytes(), image.size[0], image.size[1], QImage.Format_ARGB32)
                else:
                    # Convert the image to RGBA first if it's not
                    rgba_image = image.convert("RGBA")
                    qimage = QImage(rgba_image.tobytes(), rgba_image.size[0], rgba_image.size[1], QImage.Format_ARGB32)

                pixmap = QPixmap.fromImage(qimage)
            else:
                return  # If the image is neither QPixmap nor PIL Image, do nothing

            # Resize and reposition the overlay window to match the image size
            self.resize(pixmap.size())
            self.move(self.worker.xCord, self.worker.yCord)  # Adjust the position as needed

            # Display the image
            label = QtWidgets.QLabel(self)
            label.setPixmap(pixmap)
            label.resize(pixmap.size())
            label.show()
        else:
            self.hide()  # Hide the overlay if no image is passed


        
   
    def on_tab_press(self, event):
        #print(event.event_type)
        if event.event_type == 'down':
            # Key is pressed down
            if not GameOverlay.tab_down_key:
                # If the key was not already down, set it to down and capture the screen
                GameOverlay.tab_down_key = True
                print("Tab key pressed down.")
                self.capture_screen()
        elif event.event_type == 'up':
            # Key is released
            GameOverlay.tab_down_key = False
            print("Tab key released.")

    def capture_screen(self):
        """Capture the screen and save it to a file, cropped to the overlay's geometry."""
        print("Capture the screen")
        # Get the geometry of the overlay window
        geometry = self.geometry()
        x, y, width, height = geometry.x(), geometry.y(), geometry.width(), geometry.height()
        time.sleep(0.15)    #Too fast
        # Capture the specified region
        screenshot = pyautogui.screenshot(region=(x, y, width, height))
        #screenshot.save('screenshot.png')  # Save the screenshot
        #print("saving")
        self.find_rectangle_by_border_color(screenshot)
        
    def find_rectangle_by_border_color(self, pil_image):
        # Check if pil_image is empty
        if pil_image is None:
            raise ValueError("The image is empty or not loaded correctly.")

        # Convert the PIL Image to a NumPy array
        image_cv = cv2.cvtColor(np.array(pil_image), cv2.COLOR_RGB2BGR)
        

        # RGB color to search for (as provided earlier)
        target_rgb_color = (190, 133, 81)

        # Convert the RGB color to BGR color format (OpenCV uses BGR)
        target_bgr_color = target_rgb_color[::-1]

        # Set a threshold for color matching
        # You may need to adjust this if your color match needs to be more or less strict
        thresholdMin = 80
        thresholdMax = 20

        # Create a mask where the color matches
        min_bgr_color = np.array([max(target_bgr_color[0]-thresholdMin, 0),
                                   max(target_bgr_color[1]-thresholdMin, 0),
                                   max(target_bgr_color[2]-thresholdMin, 0)])
        max_bgr_color = np.array([min(target_bgr_color[0]+thresholdMax, 255),
                                   min(target_bgr_color[1]+thresholdMax, 255),
                                   min(target_bgr_color[2]+thresholdMax, 255)])
        

        # Find the color within the specified threshold
        color_mask = cv2.inRange(image_cv, min_bgr_color, max_bgr_color)
        if False:
            PrevewImage = color_mask
            # Display the image with rectangles drawn
            cv2.imshow('Image with Rectangles', PrevewImage)
            cv2.waitKey(0)
            cv2.destroyAllWindows()
            
        # Use the mask to extract the contour/rectangle
        # You can use cv2.findContours to find the contours of the rectangles
        contours, _ = cv2.findContours(color_mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)

        largest_area = 0
        largest_rectangle = None
        rectangleList = []
        
        for cnt in contours:
            x, y, w, h = cv2.boundingRect(cnt)
            area = w * h

            # Check if the rectangle meets the size criteria
            if w >= 20 and h >=20:
                if area > largest_area:
                    largest_area = area
                    largest_rectangle = (x, y, w, h)
                rectangleList.append(RectanglesData(x, y, w, h))
                # Draw a red rectangle on the image
                #cv2.rectangle(image_cv, (x, y), (x + w, y + h), (0, 0, 255), 2)


        # Print the coordinates of the largest rectangle
        print(largest_rectangle)
        rectangleList.sort(key=lambda rect: rect.area())
        
        
        #Finds the modes                                                
        modeSquares = {}
        for x in rectangleList:
            key = f"{x.w}x{x.h}"
            if key in modeSquares:
                modeSquares[key].append(x)
            else:
                modeSquares[key] = [x]

        
        if True:
            maxlen=0
            maxSquare = NULL
            # Print the modeSquares dictionary
            for key, value in modeSquares.items():
                print(f"{key}: {len(value)} rectangles")
                if maxlen < len(value):
                    maxlen = len(value)
                    maxSquare = value[0]
                
            # Print the sorted list
            for rect in rectangleList:
                print(f'Rectangle at ({rect.x}, {rect.y}) with width {rect.w} and height {rect.h} - Area: {rect.area()}')
                
            # Extract widths and heights
            widths = [rect.w for rect in rectangleList]
            heights = [rect.h for rect in rectangleList]
            # Find the mode of widths and heights
            try:
                width_mode = statistics.mode(widths)
            except statistics.StatisticsError:
                width_mode = "No unique mode"

            try:
                height_mode = statistics.mode(heights)
            except statistics.StatisticsError:
                height_mode = "No unique mode"
                
            # Print the mode of widths and heights
            print(f'Mode of widths: {width_mode}')
            print(f'Mode of heights: {height_mode}')
            PrevewImage = image_cv
            
            
            DebugImages=".\\Match"
            if os.path.exists(DebugImages):
                shutil.rmtree(DebugImages)
            os.mkdir(DebugImages)
            offbyw = maxSquare.w * .2
            offbyh = maxSquare.h * .2
            threshold = 0.40            # Determains how much we pass by
            count =0
            imageList = []
            for rectangle in rectangleList:                       #This area of code is slow and needs to be fixed at some point
                count = count +1
                if  ((maxSquare.w - offbyw < rectangle.w and maxSquare.w + offbyw > rectangle.w ) and (maxSquare.h - offbyh < rectangle.h and maxSquare.h + offbyh > rectangle.h )):
                #if modeSquare.w == x.w and modeSquare.h == x.h:
                    
                    
                    max_val = NULL
                    min_val = NULL
                    itemname = NULL
                    resultcheck=NULL
                    for item in self.items_list:
                        template_img = self.bytes_to_image(item.image, count)
                        if template_img is not NULL:
                            #offset = rectangle.w - rectangle.h                                                  #This is kinda a hack to fix the ishue with the bars overlaping the bottom of the item
                            offset = 0
                            
                            template_resized = cv2.resize(template_img, (rectangle.w, rectangle.h + offset))      # returns a comparison image between the region of interest and the item image
                            
                            template_resized = template_resized[:-(offset+1), :]                                      # Chop off garbag data from the 3 bars at the bottom of image
                            
                            roi = image_cv[rectangle.y:rectangle.y + rectangle.h, rectangle.x:rectangle.x + rectangle.w]         # Selects a regian of intrest from the image
                            
                            # Perform template matching   #TODO Check to make sure we are using the COLOR image
                            result = cv2.matchTemplate(roi, template_resized, cv2.TM_CCOEFF_NORMED)                         #TODO adjust this it is picking up invalid pixels durring the compare display a image showing what pixels are matching each image
                            min_valTemp, max_valTemp, min_locTemp, max_locTemp = cv2.minMaxLoc(result)
                            if (max_val<max_valTemp):
                                result_img, match_score = self.visualize_template_matching(roi, template_resized)
                                print(match_score)
                                PathTemp =  os.path.join(DebugImages, f"match{str(count)}")
                                if not os.path.exists(PathTemp):
                                    os.mkdir(PathTemp)                                
                                PathTemp =  os.path.join(DebugImages, f"match{str(count)}", f"{item.DeviceName}-{str(match_score)}.jpg")
                                cv2.imwrite(PathTemp, result_img)                         #Note you need to end the path with .jpg or else it will crash without giving an error -_-
                                #cv2.imshow('Pixel Matching Visualization', result_img)
                                
                                #cv2.waitKey(0)
                                #cv2.destroyAllWindows()
                                
                                max_val = max_valTemp
                                min_val = min_valTemp
                                itemname = item
                                #cv2.normalize(result, result, 0, 1, cv2.NORM_MINMAX)
                                resultcheck = result
                                
                      
                    if (max_val >= threshold):
                        print(f'Match {count:<5} name {itemname.DeviceName:<32} max val {max_val:<25} min val {min_val:<25} link {itemname.itemIcon_URL:<30}')  
                        
                        #cv2.imshow('Matching Result', resultcheck)
                        #time.sleep(1)
                        #cv2.destroyAllWindows()
                        
                        cv2.rectangle(PrevewImage, (rectangle.x, rectangle.y), (rectangle.x + rectangle.w, rectangle.y + rectangle.h), (0, 255, 0), 2)
                        cv2.putText(PrevewImage, f'Match {count}', (rectangle.x+5, rectangle.y+5), cv2.FONT_HERSHEY_SIMPLEX, .5, (200, 200, 200), 1, cv2.LINE_AA)
                    
                    temp =1
            
                    
            
            # Display the image with rectangles drawn
            cv2.imshow('Image with Rectangles', PrevewImage)
            cv2.waitKey(0)
            cv2.destroyAllWindows()

        return largest_rectangle
        
    def find_image_in_screenshot(screenshot_cv, webp_image_cv):
        # Apply template matching with the mask if your image has transparency
        # If your webp_image_cv doesn't have an alpha channel, you can omit the mask part
        result = cv2.matchTemplate(screenshot_cv, webp_image_cv, cv2.TM_CCOEFF_NORMED)
    
        # Threshold and position detection remains the same as in the previous example
        min_val, max_val, min_loc, max_loc = cv2.minMaxLoc(result)
        if max_val > 0.8:  # Adjust the threshold as necessary
            top_left = max_loc
            print(f"Image found at position: {top_left}")
        else:
            print("Image not found.")

    def on_i_press(self, event):
        self.isItemMenueUp=True
        
    def bytes_to_image(self, byte_data, count):
        if byte_data is not NULL:
            try:
                nparr = np.frombuffer(byte_data, np.uint8)
                img = cv2.imdecode(nparr, cv2.IMREAD_COLOR)
        
                return img
            except:
                return NULL
                #print(f"error with data: {count}")
        return NULL
    
    def visualize_template_matching(self, roi, template_resized):
        """
        Perform template matching and create a visualization of matching/mismatching pixels
    
        Args:
        roi (numpy.ndarray): Region of Interest image
        template_resized (numpy.ndarray): Template image to match
    
        Returns:
        numpy.ndarray: Visualization image with mismatched pixels highlighted in red
        float: Matching score
        """
        # Ensure both images are the same size
        if roi.shape[:2] != template_resized.shape[:2]:
            print("Warning: ROI and template sizes do not match. Resizing template.")
            template_resized = cv2.resize(template_resized, (roi.shape[1], roi.shape[0]))
    
        # Perform template matching
        result = cv2.matchTemplate(roi, template_resized, cv2.TM_CCOEFF_NORMED)
    
        # Get the matching score
        min_val, max_val, min_loc, max_loc = cv2.minMaxLoc(result)
        
    
        # Create a visualization image
        visualization = roi.copy()
    
        # Create a mask of absolute pixel differences
        diff = cv2.absdiff(roi, template_resized)
    
        # Convert difference to grayscale if it's a color image
        if len(diff.shape) == 3:
            diff_gray = cv2.cvtColor(diff, cv2.COLOR_BGR2GRAY)
        else:
            diff_gray = diff
    
        # Threshold to identify significant differences
        # You can adjust this threshold to make it more or less sensitive
        threshold = 30  # Adjust this value as needed
        _, diff_mask = cv2.threshold(diff_gray, threshold, 255, cv2.THRESH_BINARY)
    
        # Create a color mask for mismatched pixels
        color_mask = np.zeros_like(visualization)
        color_mask[diff_mask > 0] = [0, 0, 255]  # Red color for mismatched pixels
    
        # Blend the original image with the red mask
        alpha = 0.5  # Transparency of the red overlay
        visualization = cv2.addWeighted(visualization, 1, color_mask, alpha, 0)
          # Resize images to have the same height
        max_height = max(roi.shape[0], template_resized.shape[0], visualization.shape[0])
    
        # Resize and maintain aspect ratio
        def resize_image(roi, max_height):                                #This may not be proper to have methodes inside of methodes but I am sick of junking up my class
            """
            Resize image to specified height and pad with black pixels if needed
    
            Args:
            img (numpy.ndarray): Input image
            height (int): Desired height
    
            Returns:
            numpy.ndarray: Resized and padded image
            """
            # Calculate current aspect ratio
            aspect_ratio = roi.shape[1] / roi.shape[0]
        
            # Calculate new width while maintaining aspect ratio
            new_width = int(max_height * aspect_ratio)
    
            # Resize the image
            resized_img = cv2.resize(roi, (new_width, max_height))
    
            # If the resized image is shorter than the target width, pad with black pixels
            if resized_img.shape[1] < max_height:
                # Calculate padding width
                pad_width = max_height - resized_img.shape[1]
        
                # Create a black padding
                if len(resized_img.shape) == 3:  # Color image
                    pad = np.zeros((max_height, pad_width, resized_img.shape[2]), dtype=resized_img.dtype)
                else:  # Grayscale image
                    pad = np.zeros((max_height, pad_width), dtype=resized_img.dtype)
        
                # Concatenate the resized image with black padding
                resized_img = np.hstack([resized_img, pad])
    
            return resized_img
    
        roi_resized = resize_image(roi, max_height)
        template_resized_resized = resize_image(template_resized, max_height)
        visualization_resized = resize_image(visualization, max_height)
    
        # Horizontally stitch the images
        stitched_image = np.hstack([visualization_resized, roi_resized, template_resized_resized])
    
        return stitched_image, max_val                       
          

class RectanglesData:
    
    def __init__(self, x, y, w, h):
        self.x = x
        self.y = y
        self.w = w
        self.h = h
        self.item = NULL                             # This stores what item it is
        self.god = NULL                                     # What god the player is
        self.other = NULL                                   # if it is another object that we care about
        
    def area(self):
        return self.w * self.h
